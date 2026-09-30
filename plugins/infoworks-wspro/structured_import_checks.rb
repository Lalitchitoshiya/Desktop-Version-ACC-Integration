require_relative 'typed_import_checks'
#
# Mock test suite for structured values: WSStructure fields (pump triplets, pump
# station pump lists, valve curve points) and numeric arrays. Checks the CSV
# encode/decode codec, full round-trip import, write order, rollback on changed
# data, and rejection of legacy/malformed cells and missing pump references.
# Extends the fakes from typed_import_checks.rb; no real WS Pro data is touched.
require_relative 'csv_values'
# Structured import checks.
module CCTechStructureChecks
  # Fake field definition with optional sub-fields and a read-only flag.
  Field=Struct.new(:name,:data_type,:fields,:readonly) do
    def read_only?; !!readonly; end
  end
  # Fake WS Pro structure: a resizable list of record hashes.
  class Structure
    attr_reader :rows
    def initialize(rows=[]); @rows=rows; end
    def length;@rows.length;end
    def length=(n);@rows=Array.new(n){{}};end
    def [](i);@rows[i];end
    def each(&block);@rows.each(&block);end
    def write;end
  end
  # Fake network driven by field definitions: new rows get empty structures, the
  # table creation order is recorded, and 'corrupt' alters pump data on read-back.
  class Network < CCTechImportChecks::Network
    attr_accessor :definitions,:corrupt,:write_order
    def initialize(definitions)
      super('');@definitions=definitions;@write_order=[]
      definitions.each_key { |table| @data[table] ||= [] }
    end
    def table(name);CCTechImportChecks::Table.new(@definitions.fetch(name));end
    def new_row_object(table)
      row=CCTechImportChecks::Row.new(self,table)
      @definitions[table].each do |field|
        row[field.name]=Structure.new if field.data_type.start_with?('WSStructure')
      end
      @write_order << table
      row
    end
    def row_objects(table)
      values=super(table)
      if @corrupt && table=='wn_pump' && !values.empty?
        values.first['triplets'][0]['head']=999
      end
      values
    end
  end
  # Fake app using the definition-driven network.
  class App < CCTechImportChecks::App
    def initialize(defs);@current_network=Network.new(defs);end
  end
  # Runs every scenario; each check raises with its name if it fails.
  def self.run
    count=0;check=lambda{|ok,msg|raise msg unless ok;puts "PASS: #{msg}";count+=1}
    # Destination schema used by the fixtures.
    scalar=lambda{|n,t|Field.new(n,t,nil,false)}
    triplets=Field.new('triplets','WSStructure',[scalar.call('flow','Double'),scalar.call('head','Double'),scalar.call('power','Double')],false)
    pumps=Field.new('pumps','WSStructure',[scalar.call('pump_curve_id','String'),scalar.call('duty_flow','Double')],false)
    curve=Field.new('curve','WSStructure',[scalar.call('x','Double'),scalar.call('y','Double')],false)
    defs={
      'wn_node'=>[scalar.call('node_id','String'),scalar.call('x','Double'),scalar.call('y','Double'),scalar.call('z','Double')],
      'wn_pipe'=>[scalar.call('us_node_id','String'),scalar.call('ds_node_id','String'),scalar.call('link_suffix','String'),scalar.call('length','Double'),scalar.call('diameter','Double')],
      'wn_pump'=>[scalar.call('id','String'),triplets],
      'wn_pst'=>[scalar.call('us_node_id','String'),scalar.call('ds_node_id','String'),scalar.call('link_suffix','String'),pumps,scalar.call('bends','Array:Double')],
      'wn_valve_curve'=>[scalar.call('curve_id','String'),curve]
    }
    # Codec checks: encoded cells contain no commas/newlines and decode losslessly.
    encoded=CCTechCsvValues.encode(triplets,Structure.new([{'flow'=>1.0,'head'=>20.0,'power'=>3.0}]))
    check.call(!encoded.include?(',')&&!encoded.include?("\n"),'Structured cells remain compatible with sectioned CSV')
    check.call(CCTechCsvValues.decode(encoded)['rows'][0]['head']==20.0,'Exporter preserves pump curve points')
    text="note,with\nnew line"
    check.call(CCTechCsvValues.decode(CCTechCsvValues.encode(scalar.call('notes','String'),text))==text,'Text delimiters/newlines preserved by codec')
    # Empty structures work without sub-field metadata; populated ones do not.
    absent_schema=Field.new('alt_customer_points','WSStructure',nil,false)
    empty=CCTechCsvValues.encode(absent_schema,Structure.new)
    check.call(CCTechCsvValues.decode(empty)=={'kind'=>'structure','rows'=>[]},'Empty structure exports without child metadata')
    check.call(CCTechTypedImport.convert_field(empty,{'type'=>'WSStructure','fields'=>{},'read_only'=>false})=={'kind'=>'structure','rows'=>[]},'Empty structure import preserves zero records without child metadata')
    rejected=false
    begin;CCTechCsvValues.encode(absent_schema,Structure.new([{'value'=>1}]));rescue RuntimeError => e;rejected=e.message.include?('1 populated record');end
    check.call(rejected,'Populated structure with unavailable schema still blocks export')
    rejected=false
    begin;CCTechTypedImport.convert_field(encoded,{'type'=>'WSStructure','fields'=>{},'read_only'=>false});rescue RuntimeError;rejected=true;end
    check.call(rejected,'Populated structure with unavailable destination schema still blocks import')
    # Plan with a pump station listed before the pump and nodes it depends on.
    source='structured fixture'
    plan={'mappingVersion'=>'wspro-structured-v3','state'=>'PreflightPassed','blockers'=>[],
      'unitsPolicy'=>'Native units and CRS explicitly confirmed for this source and target','sourceSha256'=>Digest::SHA256.hexdigest(source).upcase,
      'rows'=>[
        {'table'=>'wn_pst','values'=>{'us_node_id'=>'N1','ds_node_id'=>'N2','link_suffix'=>'1',
          'pumps'=>CCTechCsvValues.encode(pumps,Structure.new([{'pump_curve_id'=>'P1','duty_flow'=>1.0}])),
          'bends'=>CCTechCsvValues.encode(scalar.call('bends','Array:Double'),[0.0,1.0,2.0,3.0])}},
        {'table'=>'wn_pump','values'=>{'id'=>'P1','triplets'=>encoded}},
        {'table'=>'wn_node','values'=>{'node_id'=>'N1','x'=>0.0,'y'=>0.0,'z'=>1.0}},
        {'table'=>'wn_node','values'=>{'node_id'=>'N2','x'=>2.0,'y'=>3.0,'z'=>1.0}},
        {'table'=>'wn_valve_curve','values'=>{'curve_id'=>'C1','curve'=>CCTechCsvValues.encode(curve,Structure.new([{'x'=>0.0,'y'=>1.0}]))}}
      ]}
    # Happy path: all rows committed, pumps created before stations, one rollback.
    app=App.new(defs);expected=CCTechTargetInspection.identity(app)
    result=CCTechTypedImport.run(JSON.generate(plan),source,app,expected,lambda{|*args|true},lambda{false})
    check.call(result['state']=='Committed'&&result['rows']==5,'Pump, station, curves and geometry round trip committed')
    check.call(app.current_network.write_order.index('wn_pump')<app.current_network.write_order.index('wn_pst'),'Pump definitions precede station creation')
    check.call(app.current_network.rollbacks==1,'Structured trial transaction verifies rollback')
    # A read-back difference in pump points rolls back the whole import.
    app=App.new(defs);app.current_network.corrupt=true
    result=CCTechTypedImport.run(JSON.generate(plan),source,app,expected,lambda{|*args|true},lambda{false})
    check.call(result['state']=='RolledBack'&&app.current_network.data.values.all?(&:empty?),'Changed curve point rolls back the complete import')
    # Old exports that wrote a structure's description instead of its records.
    bad=Marshal.load(Marshal.dump(plan));bad['rows'][1]['values']['triplets']='#<WSStructure:0x123>'
    app=App.new(defs)
    begin;CCTechTypedImport.validate_plan!(bad,source,app,expected);raise 'Lost structure accepted'
    rescue CCTechTypedImport::CompatibilityError => e
      check.call(e.message.include?('re-export')&&app.current_network.begins==0,'Legacy structure descriptions block before mutation')
    end
    # A station referencing an undefined pump is refused.
    bad=Marshal.load(Marshal.dump(plan));bad['rows'][0]['values']['pumps']=CCTechCsvValues.encode(pumps,Structure.new([{'pump_curve_id'=>'Missing','duty_flow'=>1.0}]))
    begin;CCTechTypedImport.validate_plan!(bad,source,app,expected);raise 'Missing reference accepted'
    rescue RuntimeError => e
      check.call(e.message.include?('Unresolved station'),'Missing pump reference blocks before mutation')
    end
    # A structure cell with the encoding prefix but invalid content is refused.
    bad=Marshal.load(Marshal.dump(plan));bad['rows'][1]['values']['triplets']='CCTECH_JSON_V1:invalid!'
    begin;CCTechTypedImport.validate_plan!(bad,source,app,expected);raise 'Malformed encoded cell accepted'
    rescue CCTechTypedImport::CompatibilityError
      check.call(app.current_network.begins==0,'Malformed encoded structure blocks')
    end
    # Legacy semicolon-separated arrays are parsed as JSON, never evaluated.
    legacy=CCTechTypedImport.convert_field('[1.5; 2.5]',{'type'=>'Array:Double','fields'=>{},'read_only'=>false})
    check.call(legacy['values']==[1.5,2.5],'Legacy numeric arrays use safe parsing, not evaluation')
    puts "#{count} structured import checks passed; mocks only."
  end
end
# Run the checks when this file is loaded (curve_import_checks.rb loads it too).
CCTechStructureChecks.run
