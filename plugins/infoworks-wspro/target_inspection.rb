# Read-only target inspection, compatible with embedded Ruby 2.4.
require 'digest'
require 'json'
require_relative 'csv_values'
module CCTechTargetInspection
  CURVE_TABLES = ['wn_valve_curve','wn_prd_curve'].freeze
  def self.curves(net, name)
    fields=net.table(name).fields.sort_by { |f| f.name }
    records=net.row_objects(name).map do |row|
      fields.each_with_object({}) { |field, result| result[field.name]=CCTechCsvValues.capture(field,row[field.name]) }
    end
    ids=records.map { |r| r['curve_id'] }
    raise "Invalid or duplicate curve ID in #{name}" unless ids.all? { |id| id.is_a?(String) && !id.empty? } && ids.uniq.length==ids.length
    records.sort_by { |r| r['curve_id'] }
  end
  def self.curve_hash(net,name)
    Digest::SHA256.hexdigest(JSON.generate(curves(net,name))).upcase
  end
  def self.identity(app)
    net = app.current_network
    raise 'No active network' if net.nil?
    mo = net.model_object
    db = app.current_database
    guid = db.guid.to_s.delete('{}').downcase
    raise 'Database GUID unavailable' unless guid =~ /\A[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}\z/
    id = mo.id
    kind = mo.type.to_s
    raise 'Network ID/type unavailable' unless id.is_a?(Integer) && id > 0 && !kind.empty?
    {'databaseGuid'=>guid, 'networkType'=>kind, 'networkId'=>id}
  end

  def self.snapshot(app)
    result = {'identity'=>nil, 'tables'=>[], 'errors'=>[]}
    begin
      result['identity'] = identity(app)
      net = app.current_network
      names = net.table_names
      raise 'Invalid table enumeration' unless names.is_a?(Array) && names.length.between?(2, 512) &&
        names.all? { |n| n.is_a?(String) && n.length.between?(1,128) } && names.uniq.length == names.length
      names.sort.each do |name|
        rows = nil
        begin
          collection = net.row_objects(name)
          raise 'Unreadable table' if collection.nil?
          rows = collection.length
          raise 'Invalid row count' unless rows.is_a?(Integer) && rows >= 0
        rescue StandardError
          result['errors'] << "Cannot count target table #{name}"
        end
        entry={'name'=>name, 'rows'=>rows}
        if rows && rows>0 && CURVE_TABLES.include?(name)
          begin
            entry['curveFingerprint']=curve_hash(net,name)
          rescue StandardError => e
            result['errors'] << "Cannot inspect target curves #{name}: #{e.message}"
          end
        end
        result['tables'] << entry
      end
      raise 'Active target changed during inspection' unless identity(app) == result['identity']
      raise 'Table schema changed during inspection' unless app.current_network.table_names.sort == names.sort
    rescue StandardError => e
      result['errors'] << ('Target inspection unavailable: ' + e.class.to_s + ': ' + e.message.to_s[0, 240])
    end
    result
  end
end
