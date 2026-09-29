# Typed importer: explicit confirmation and durable single-use claim required.
require 'json'
require 'digest'
require_relative 'target_inspection'
require_relative 'csv_values'
module CCTechTypedImport
  def self.empty_target!(app, expected, baseline=nil)
    snapshot = CCTechTargetInspection.snapshot(app)
    raise 'Target identity changed or inspection failed' unless snapshot['identity'] == expected &&
      snapshot['errors'].empty? && !snapshot['tables'].empty?
    populated=snapshot['tables'].reject { |t| t['rows'] == 0 || (CCTechTargetInspection::CURVE_TABLES.include?(t['name']) && t['curveFingerprint']) }
    raise 'Target contains network objects or unverified curves: '+populated.map { |t| t['name']+'='+t['rows'].to_s }.join(', ') unless populated.empty?
    raise 'Original target curves changed; close and rerun Load from ACC' if baseline && snapshot['tables'] != baseline['tables']
    snapshot
  end

  NODE_TABLES = ['wn_node','wn_transfer_node','wn_fixed_head','wn_reservoir'].freeze
  REQUIRED = {
    'wn_transfer_node'=>['node_id','x','y','z'],
    'wn_node'=>['node_id','x','y','z'], 'wn_fixed_head'=>['node_id','x','y'],
    'wn_reservoir'=>['node_id','x','y'],
    'wn_pipe'=>['us_node_id','ds_node_id','link_suffix','length','diameter'],
    'wn_pst'=>['us_node_id','ds_node_id','link_suffix'], 'wn_pump'=>['id'],
    'wn_valve_curve'=>['curve_id'], 'wn_prd_curve'=>['curve_id']
  }.freeze
  class CompatibilityError < StandardError
    attr_reader :blockers
    def initialize(blockers)
      @blockers=blockers; super(blockers.join("; "))
    end
  end
  def self.identity_fields(table)
    return ['us_node_id','ds_node_id','link_suffix'] if ['wn_pipe','wn_pst'].include?(table)
    return ['node_id'] if NODE_TABLES.include?(table)
    table=='wn_pump' ? ['id'] : ['curve_id']
  end
  def self.describe(field,depth=0)
    raise 'Destination schema nesting exceeds limit' if depth>4
    children=field.fields if field.respond_to?(:fields)
    {'type'=>field.data_type,'read_only'=>(field.respond_to?(:read_only?) && field.read_only?),
     'fields'=>children ? children.map { |f| [f.name,describe(f,depth+1)] }.to_h : {}}
  end
  def self.convert_field(value,definition,depth=0)
    raise 'Nested structure exceeds limit' if depth>4
    value=CCTechCsvValues.decode(value)
    raise 'Read-only destination field' if definition['read_only']
    return nil if value.nil?
    type=definition['type']
    if type.start_with?('WSStructure')
      raise 'Source structure records missing; re-export and publish with the updated script' unless value.is_a?(Hash) && value['kind']=='structure' && value['rows'].is_a?(Array)
      raise 'Structure exceeds row limit' if value['rows'].length>CCTechCsvValues::LIMIT
      fields=definition['fields']
      raise 'Destination structure schema unavailable' if fields.empty? && !value['rows'].empty?
      rows=value['rows'].map do |row|
        raise 'Structure subfield schema differs from source' unless row.is_a?(Hash) && row.keys.sort==fields.keys.sort
        row.each_with_object({}) { |(key,v),result| result[key]=convert_field(v,fields[key],depth+1) }
      end
      {'kind'=>'structure','rows'=>rows}
    elsif type.start_with?('Array:')
      # Desktop exports before CCTECH_JSON_V1 (commits 6b67601/fb36639) wrote arrays with commas
      # replaced by semicolons; publications made then remain in ACC, so keep parsing them.
      if value.is_a?(String) && value.start_with?('[')
        value={'kind'=>'array','values'=>JSON.parse(value.tr(';',','))}
      end
      raise 'Numeric array records missing' unless value.is_a?(Hash) && value['kind']=='array' && value['values'].is_a?(Array) && value['values'].length<=CCTechCsvValues::LIMIT
      subtype=type.split(':',2)[1]
      raise 'Unsupported array element type' unless ['Double','Long'].include?(subtype)
      {'kind'=>'array','values'=>value['values'].map { |v| convert(v,subtype) }}
    else
      convert(value,type)
    end
  end
  def self.assign(container,field,value)
    if value.is_a?(Hash) && value['kind']=='structure'
      target=container[field]
      raise "Destination structure unavailable: #{field}" unless target.respond_to?(:length=) && target.respond_to?(:write)
      target.length=value['rows'].length
      value['rows'].each_with_index do |record,index|
        record.sort_by { |name,_| name.end_with?('_flag') ? 1 : 0 }.each { |name,v| assign(target[index],name,v) }
      end
      target.write
    elsif value.is_a?(Hash) && value['kind']=='array'
      container[field]=value['values']
    else
      container[field]=value
    end
  end
  def self.observed(value,expected)
    if expected.is_a?(Hash) && expected['kind']=='structure'
      raise 'Structure row count differs after write' unless value && value.length==expected['rows'].length
      {'kind'=>'structure','rows'=>expected['rows'].each_with_index.map do |record,index|
        record.each_with_object({}) { |(field,v),row| row[field]=observed(value[index][field],v) }
      end}
    elsif expected.is_a?(Hash) && expected['kind']=='array'
      {'kind'=>'array','values'=>value}
    else
      value
    end
  end
  def self.schema(net, tables)
    tables.uniq.sort.each_with_object({}) do |table,result|
      raise "Unknown destination table: #{table}" unless net.table_names.include?(table)
      fields={}
      net.table(table).fields.each do |field|
        raise "Duplicate destination field: #{table}.#{field.name}" if fields.key?(field.name)
        fields[field.name]=describe(field)
      end
      result[table]=fields
    end
  end
  def self.schema_hash(net, plan)
    definitions=schema(net,plan.fetch('rows').map { |r| r.fetch('table') })
    Digest::SHA256.hexdigest(JSON.generate(definitions.map { |t,f| [t,f.sort] })).upcase
  end
  def self.convert(value, type)
    text=value.to_s
    case type
    when 'String','Flag'
      raise 'Expected text value' unless value.is_a?(String)
      raise 'Invalid text/control value' if text.length>65536 || text =~ /[\x00-\x08\x0b\x0c\x0e-\x1f]/
      text
    when 'Double','Single'
      raise 'Invalid numeric syntax' unless text =~ /\A[+-]?(?:[0-9]+(?:\.[0-9]*)?|\.[0-9]+)(?:[eE][+-]?[0-9]+)?\z/
      number=Float(text)
      raise 'Nonfinite/out-of-range number' unless number.finite?
      raise 'Numeric underflow' if number==0 && text.split(/[eE]/).first =~ /[1-9]/
      if type=='Single'
        original=number
        number=[number].pack('f').unpack('f').first
        raise 'Single precision underflow' if original!=0 && number==0
        raise 'Single precision overflow' unless number.finite?
      end
      number
    when 'Short','Long'
      raise 'Expected integer' unless text =~ /\A[+-]?[0-9]+\z/
      number=Integer(text,10); bits=type=='Short' ? 16 : 32
      raise 'Integer out of range' unless number.between?(-(2**(bits-1)),2**(bits-1)-1)
      number
    when 'Boolean'
      return true if ['true','1','y','yes'].include?(text.downcase)
      return false if ['false','0','n','no'].include?(text.downcase)
      raise 'Expected explicit Boolean true/false or 1/0'
    else
      raise "Unsupported destination type #{type.inspect}; requires dedicated reconstruction"
    end
  end
  def self.validate_plan!(plan, source, app, expected)
    raise 'Unsupported or blocked import plan' unless plan['mappingVersion'] == 'wspro-structured-v3' &&
      plan['state'] == 'PreflightPassed' && plan['blockers'].is_a?(Array) && plan['blockers'].empty? &&
      plan['unitsPolicy'] == 'Native units and CRS explicitly confirmed for this source and target'
    raise 'Source checksum changed' unless Digest::SHA256.hexdigest(source).upcase == plan['sourceSha256']
    rows=plan.fetch('rows')
    raise 'Zero or excessive rows' unless rows.is_a?(Array) && rows.length.between?(1,100000)
    net=app.current_network
    ['transaction_begin','transaction_rollback','transaction_commit','new_row_object'].each do |method|
      raise "Required WS Pro transaction method unavailable: #{method}" unless net.respond_to?(method)
    end
    definitions=schema(net,rows.map { |entry| entry.fetch('table') })
    errors={}; identities={}; nodes={}
    converted=rows.map do |entry|
      table=entry.fetch('table'); raw=entry.fetch('values'); values={}
      required=REQUIRED.fetch(table) { raise "Unsupported table identity/dependencies: #{table}" }
      required.each { |field| raise "Missing required field: #{table}.#{field}" unless raw.key?(field) }
      raw.each do |field,value|
        begin
          type=definitions[table].fetch(field) { raise 'Field does not exist in the installed WS Pro schema' }
          values[field]=convert_field(value, CCTechTargetInspection::CURVE_TABLES.include?(table) && net.row_objects(table).any? { |r| r['curve_id']==raw['curve_id'] } ? type.merge('read_only'=>false) : type)
        rescue StandardError => e
          message="#{table}.#{field}: #{e.message}"
          raise 'Too many distinct destination compatibility errors' if errors.length>=127 && !errors.key?(message)
          errors[message]=(errors[message] || 0)+1
        end
      end
      id_fields=identity_fields(table)
      id_fields.each do |field|
        value=values[field]
        raise "Invalid identity: #{table}.#{field}" unless (field=='link_suffix' && value.is_a?(Integer) && value>=0) || (value.is_a?(String) && !value.empty? && value.length<=128 && value==value.strip)
      end if id_fields.all? { |f| values.key?(f) }
      key=[table]+id_fields.map { |field| values[field] }
      raise 'Duplicate mapped identity' if identities[key]; identities[key]=true
      if NODE_TABLES.include?(table)
        raise 'Duplicate node identity across types' if nodes[values['node_id']]
        nodes[values['node_id']]=true
      elsif ['length','diameter'].all? { |f| values.key?(f) }
        raise 'Nonpositive pipe dimension' unless ['length','diameter'].all? { |f| values[f].is_a?(Numeric) && values[f]>0 }
      end
      {'table'=>table,'key'=>entry['key'],'values'=>values}
    end
    raise CompatibilityError.new(errors.map { |message,count| "#{message} (#{count} rows)" }) unless errors.empty?
    converted.select { |r| ['wn_pipe','wn_pst'].include?(r['table']) }.each do |entry|
      raise 'Unresolved pipe endpoint' unless ['us_node_id','ds_node_id'].all? { |f| nodes[entry['values'][f]] }
    end
    converted.each do |entry|
      field=entry['table']=='wn_pump' ? 'triplets' : ['wn_valve_curve','wn_prd_curve'].include?(entry['table']) ? 'curve' : nil
      if field
        value=entry['values'][field]
        raise "Required structure absent: #{entry['table']}.#{field}" unless value.is_a?(Hash) && value['kind']=='structure' && (!value['rows'].empty? || (CCTechTargetInspection::CURVE_TABLES.include?(entry['table']) && entry['values']['user_defined']==false))
      end
    end
    pumps=converted.select { |r| r['table']=='wn_pump' }.map { |r| r['values']['id'] }
    converted.select { |r| r['table']=='wn_pst' }.each do |station|
      list=station['values']['pumps']
      raise 'Pump station must include structured pump references' unless list.is_a?(Hash) && list['kind']=='structure' && !list['rows'].empty?
      list['rows'].each { |pump| raise 'Unresolved station pump_curve_id' unless pumps.include?(pump['pump_curve_id']) }
    end
    empty_target!(app,expected)
    converted.each do |entry|
      next unless CCTechTargetInspection::CURVE_TABLES.include?(entry['table'])
      existing=CCTechTargetInspection.curves(net,entry['table']).find { |r| r['curve_id']==entry['values']['curve_id'] }
      next unless existing
      # Source blank cells are excluded by preflight. A populated target-only value is a conflict.
      differences=(existing.keys | entry['values'].keys).select do |field|
        target=existing[field]; source=entry['values'][field]
        source.nil? ? !(target.nil? || target=='') : target!=source
      end
      raise "Curve conflict: #{entry['table']} '#{entry['values']['curve_id']}' differs in #{differences.join(', ')}. No data imported." unless differences.empty?
      entry['reuse']=true
    end
    converted.sort_by { |r| ['wn_pipe','wn_pst'].include?(r['table']) ? 2 : NODE_TABLES.include?(r['table']) ? 1 : 0 }
  end

  def self.verify_rows!(app,net,rows,counts,baseline)
      # Enumerate fresh rows rather than trusting values cached on newly-created objects.
      rows.map { |r| r['table'] }.uniq.each do |table|
        actual = net.row_objects(table)
        expected_rows = rows.select { |r| r['table'] == table }
        raise 'Target count mismatch' unless actual.length == (counts[table] || 0) + (baseline['tables'].find { |t| t['name']==table } || {}) .fetch('rows',0)
        expected_rows.each do |entry|
          ids = identity_fields(table)
          matches = actual.select { |r| ids.all? { |f| r[f] == entry['values'][f] } }
          raise 'Read-back identity mismatch' unless matches.length == 1
          entry['values'].each do |field,value|
            # Compare converted destination values exactly; no unit conversion.
            raise "Read-back mismatch: #{table}.#{field}" unless observed(matches.first[field],value) == value
          end
        end
      end
      snapshot=CCTechTargetInspection.snapshot(app)
      raise 'Unexpected target rows or unreadable table after write' unless snapshot['errors'].empty? &&
        snapshot['tables'].all? { |t| t['rows'] == (counts[t['name']] || 0) + baseline['tables'].find { |b| b['name']==t['name'] }['rows'] }
      baseline['tables'].select { |t| t['rows']>0 }.each do |table|
        originals=baseline.fetch('curveRecords').fetch(table['name'])
        now=CCTechTargetInspection.curves(net,table['name'])
        raise 'Original target curves changed during import' unless originals.all? { |r| now.include?(r) }
      end
  end

  def self.run(plan_json, source, app, expected, claim, cancelled, expected_schema=nil)
    # claim must atomically persist ownership and bind exact plan bytes/source/target
    # before any write; returning false prevents execution.
    plan = JSON.parse(plan_json)
    rows = validate_plan!(plan,source,app,expected)
    raise 'Destination schema changed since preflight' if expected_schema && schema_hash(app.current_network,plan)!=expected_schema
    original_target=empty_target!(app,expected)
    raise 'Cancelled before claim' if cancelled.call
    raise 'Durable import claim refused' unless claim.call(Digest::SHA256.hexdigest(plan_json).upcase,plan['sourceSha256'],expected)
    net = app.current_network
    baseline=empty_target!(app,expected,original_target)
    baseline['curveRecords']={}
    baseline['tables'].select { |t| t['rows']>0 }.each { |t| baseline['curveRecords'][t['name']]=CCTechTargetInspection.curves(net,t['name']) }
    begun = false; committing = false; rolling_back = false; created = []; counts = {}; stage='before_transaction'; current_entry=nil; current_field=nil
    current_pass=nil; started_at=Time.now
    # In the WS Pro UI, garbage collection of discarded WS objects ends the active
    # transaction and discards its rows. Collect before each transaction and keep GC
    # paused until that transaction is committed or rolled back.
    gc_paused=false; gc_was_disabled=false
    pause_gc=lambda { GC.start; gc_was_disabled=GC.disable; gc_paused=true }
    resume_gc=lambda { GC.enable if gc_paused && !gc_was_disabled; gc_paused=false }
    begin
      2.times do |pass|
      current_pass=pass
      empty_target!(app,expected,baseline)
      raise 'Cancelled before transaction' if cancelled.call
      stage='transaction_begin'
      pause_gc.call
      begun = true
      net.transaction_begin
      rows.each do |entry|
        next if entry['reuse']
        raise 'Cancelled during import' if cancelled.call
        raise 'Active target changed during import' unless CCTechTargetInspection.identity(app) == expected
        current_entry=entry; current_field=nil; stage='create_row'
        row = net.new_row_object(entry['table'])
        raise 'Could not create target row' if row.nil?
        # Set flags after their principal values, which may otherwise reset flags.
        entry['values'].sort_by { |field,_| field.end_with?('_flag') ? 1 : 0 }.each do |field,value|
          begin
            stage='assign_field'; current_field=field
            assign(row,field,value)
          rescue StandardError => e
            raise "Destination assignment rejected: #{entry['table']}.#{field} (#{e.class}): #{e.message.to_s[0,160]}"
          end
        end
        stage='write_row'; current_field=nil
        row.write
        created << entry
        counts[entry['table']] = (counts[entry['table']] || 0) + 1
      end
      stage='verify_rows'
      verify_rows!(app,net,rows,counts,baseline)
      raise 'Cancelled before commit' if cancelled.call
      raise 'Active target changed before commit' unless CCTechTargetInspection.identity(app) == expected
      if pass == 0
        stage='qualification_rollback'; rolling_back = true
        net.transaction_rollback
        resume_gc.call
        begun = false; stage='verify_qualification_rollback'
        empty_target!(app,expected,baseline)
        rolling_back = false
        created = []; counts = {}
      else
        stage='transaction_commit'; committing = true
        net.transaction_commit
        resume_gc.call
        stage='verify_committed_rows'
        verify_rows!(app,net,rows,counts,baseline)
      end
      end
      {'state'=>'Committed','created'=>counts,'reused'=>rows.select { |r| r['reuse'] }.group_by { |r| r['table'] }.map { |t,rs| [t,rs.length] }.to_h,'verified'=>rows.group_by { |r| r['table'] }.map { |t,rs| [t,rs.length] }.to_h,'rows'=>rows.length,'message'=>'Imported geometry and supported properties verified after commit. Return to WS Pro and save the network.'}
    rescue StandardError => e
      # An exception during commit cannot prove that a commit did not happen.
      diagnostics={'stage'=>stage,'pass'=>(current_pass.nil? ? nil : (current_pass==0 ? 'qualification' : 'final')),
        'rowIndex'=>created.length,'elapsedSeconds'=>(Time.now-started_at).round(3),
        'table'=>current_entry && current_entry['table'],'key'=>current_entry && current_entry['key'],
        'field'=>current_field,'originalError'=>e.class.to_s+': '+e.message.to_s[0,600],
        'backtrace'=>(e.backtrace || [])[0,8],'createdBeforeFailure'=>counts.dup,'baselineTables'=>baseline['tables']}
      if committing || rolling_back
        diagnostics['observedTarget']=CCTechTargetInspection.snapshot(app)
        return {'state'=>'OutcomeUnknown','diagnostics'=>diagnostics,'message'=>('Uncertain '+stage+': '+e.message.to_s[0,300]+'. Do not retry import.')[0,500]}
      end
      if begun
        begin
          net.transaction_rollback
          empty_target!(app,expected,baseline)
          diagnostics['observedTarget']=CCTechTargetInspection.snapshot(app)
          return {'state'=>'RolledBack','diagnostics'=>diagnostics,'message'=>e.message.to_s[0,256],'created'=>{},'verified'=>{}}
        rescue StandardError => rollback_error
          diagnostics['rollbackError']=rollback_error.class.to_s+': '+rollback_error.message.to_s[0,600]
          diagnostics['observedTarget']=CCTechTargetInspection.snapshot(app)
          return {'state'=>'OutcomeUnknown','diagnostics'=>diagnostics,'message'=>('Import failed at '+stage+': '+e.message.to_s[0,170]+'. Rollback check failed: '+rollback_error.message.to_s[0,170]+'. Do not retry import.')[0,500]}

        end
      end
      {'state'=>'FailedBeforeWrite','diagnostics'=>diagnostics,'message'=>e.message.to_s[0,256]}
    ensure
      # Failure paths above roll back first; GC resumes only after that.
      resume_gc.call
    end
  end
end
